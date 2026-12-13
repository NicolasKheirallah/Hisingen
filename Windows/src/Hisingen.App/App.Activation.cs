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
                var (lease, raced) = TryAcquireInstanceLease();
                if (lease is not null)
                {
                    instanceLease = lease;
                    return true;
                }

                if (!raced)
                {
                    // The lock failed for a reason other than another process holding it.
                    // Degrade to the existing AppInstance-only guard instead of exiting.
                    return true;
                }

                // Two launches both observed themselves as current. Let the winner finish
                // creating its window and CLI host, then hand this launch off normally.
                await Task.Delay(TimeSpan.FromMilliseconds(750));
            }

            return await HandOffSecondLaunchAsync(instance, current, cliRequested);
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

    /// <summary>
    /// Opens the per-user instance lease. A sharing violation means another process owns it;
    /// any other failure is reported and treated as a degraded single-instance guard rather
    /// than blocking a legitimate launch.
    /// </summary>
    private (FileStream? Stream, bool Raced) TryAcquireInstanceLease()
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            var path = Path.Combine(DataDirectory, ".instance.lock");
            return (new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None), false);
        }
        catch (IOException)
        {
            return (null, true);
        }
        catch (Exception exception)
        {
            StartupLog.Write("instance-lock", exception);
            return (null, false);
        }
    }

    /// <summary>
    /// This launch is a second instance. It must not open stores, so it either hands a CLI
    /// command to the running instance or redirects its activation and exits.
    /// </summary>
    private async Task<bool> HandOffSecondLaunchAsync(
        AppInstance instance, AppInstance current, bool cliRequested)
    {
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
            // Only the launch the reader just made may take the foreground; hand that right to the
            // running instance, or Windows merely flashes its taskbar button.
            AllowSetForegroundWindow(instance.ProcessId);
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

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool AllowSetForegroundWindow(uint processId);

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
                Enqueue(() => AsyncFaults.FireAndForget("handle-protocol-activation", () => HandleProtocolActivationAsync(callback)));
            }
            else if (TryCommandUri(activation, out var command))
            {
                Enqueue(() => AsyncFaults.FireAndForget("handle-shell-link", () => HandleShellLinkAsync(
                    new ShellDeepLink(ShellDeepLinkAction.Command, command))));
            }
            else if (TryShellUri(activation, out var shellLink))
            {
                Enqueue(() => AsyncFaults.FireAndForget("handle-shell-link", () => HandleShellLinkAsync(shellLink)));
            }
            else if (TryNavigationUri(activation, out var action, out var link))
            {
                Enqueue(() => AsyncFaults.FireAndForget("handle-navigation-link", () => HandleNavigationLinkAsync(action, link)));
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
                Enqueue(() => AsyncFaults.FireAndForget("handle-jump-activation", () => HandleJumpActivationAsync(jumpToken)));
                return;
            }
        }

        Enqueue(() => AsyncFaults.FireAndForget("handle-launch-activation", () => HandleLaunchActivationAsync()));
    }

    /// <summary>
    /// A second launch can reach this instance while it is still opening stores or building
    /// its window. Showing immediately then no-ops on the still-null window and the request
    /// is lost, unlike the jump/protocol paths below which wait for startup. Wait for startup
    /// the same way, then show whatever startup produced: the main window, or the recovery
    /// window when startup failed.
    /// </summary>
    private async Task HandleLaunchActivationAsync()
    {
        bool ready;
        try
        {
            ready = await AwaitStartupReadyAsync(startupReady.Task, TimeSpan.FromSeconds(20));
        }
        catch (Exception exception)
        {
            StartupLog.Write(Identifier("activation-show", "activation show"), exception);
            ready = false;
        }

        if (!ready && IsStartupPending(startupReady.Task))
        {
            // Timed out while startup is still pending: showing now would no-op on the
            // still-null window and lose the request. Re-run the show when startup
            // actually completes instead.
            AttachStartupReadyContinuationOnce("launch", _ => ShowExpandedForPlainActivation());
            return;
        }

        Enqueue(ShowExpandedForPlainActivation);
    }

    /// <summary>Where a plain, destination-less activation lands. A connected account always
    /// gets the signed-in shell; with no account the expanded window shows whatever startup
    /// produced, which is onboarding.</summary>
    internal enum ActivationDestination
    {
        SignedInShellNow,
        ExpandedAsIs
    }

    internal static ActivationDestination PlainActivationDestination(bool anyAccountPresent) =>
        anyAccountPresent ? ActivationDestination.SignedInShellNow : ActivationDestination.ExpandedAsIs;

    /// <summary>True when any account is signed in or still remembered locally. The signed-in
    /// half already covers a selected car and a restorable default grant; the remembered list
    /// covers a labelled account whose grant exists under a non-default id.</summary>
    internal static bool AnyAccountPresentForRouting(bool isSignedIn, int rememberedAccountCount) =>
        isSignedIn || rememberedAccountCount > 0;

    /// <summary>Onboarding at launch only for a reader who never completed it and has no
    /// account. A skipped welcome leaves completion unset, so completion alone is not the
    /// gate: an existing account means the reader has already signed in once.</summary>
    internal static bool ShouldShowOnboardingAtLaunch(bool onboardingComplete, bool anyAccountPresent) =>
        !onboardingComplete && !anyAccountPresent;

    private bool HasAnyAccountForActivationRouting() =>
        AnyAccountPresentForRouting(IsSignedIn(), accounts?.Accounts.Count ?? 0);

    /// <summary>Shows the expanded window for a plain second launch and, when an account is
    /// connected, routes it to the signed-in shell (Now) instead of leaving it on Welcome.
    /// Startup has completed by the time this runs, so the restored account state is known;
    /// a failed startup still shows the recovery window through <see cref="ShowExpanded"/>.</summary>
    private void ShowExpandedForPlainActivation()
    {
        ShowExpanded();
        if (PlainActivationDestination(HasAnyAccountForActivationRouting())
            == ActivationDestination.SignedInShellNow)
        {
            window?.ShowSignedInShellForActivation();
        }
    }

    /// <summary>The compact controller's show-expanded delegate. Tray and panel opens arrive
    /// here with no destination, so a connected account routes to Now (leaving welcome
    /// onboarding first) instead of merely expanding whatever page was showing.</summary>
    private void ShowExpandedSurfaceForActivation()
    {
        compactPanel?.HidePanel();
        if (PlainActivationDestination(HasAnyAccountForActivationRouting())
            == ActivationDestination.SignedInShellNow)
        {
            window?.ShowSignedInShellForActivation();
        }

        window?.ShowExpanded();
    }

    /// <summary>The startup wait every activation kind shares; false on failure or timeout.</summary>
    internal static async Task<bool> AwaitStartupReadyAsync(Task<bool> ready, TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        try
        {
            return await ready.WaitAsync(cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>True while startup has signalled neither success nor failure yet.</summary>
    internal static bool IsStartupPending(Task<bool> ready) =>
        ready is { IsCompleted: false };

    private readonly object startupContinuationGate = new();
    private readonly HashSet<string> startupContinuationKeys = new(StringComparer.Ordinal);

    /// <summary>
    /// Attaches a one-shot continuation to startupReady for an activation whose 20-second
    /// startup wait timed out, so the request is re-run when startup completes instead of
    /// being dropped. The key makes the attachment idempotent per activation: a duplicate
    /// attach for the same key while one is pending is ignored, and the key is released
    /// when the continuation fires. The continuation runs on the dispatcher and never
    /// throws out of here.
    /// </summary>
    private void AttachStartupReadyContinuationOnce(string key, Action<bool> continuation)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(key) || continuation is null)
            {
                return;
            }

            lock (startupContinuationGate)
            {
                if (!startupContinuationKeys.Add(key))
                {
                    return;
                }
            }

            _ = startupReady.Task.ContinueWith(
                task =>
                {
                    var ready = false;
                    try
                    {
                        ready = task.IsCompletedSuccessfully && task.Result;
                    }
                    catch (Exception exception)
                    {
                        StartupLog.Write("activation-deferred", exception);
                    }

                    lock (startupContinuationGate)
                    {
                        startupContinuationKeys.Remove(key);
                    }

                    Enqueue(() =>
                    {
                        try
                        {
                            continuation(ready);
                        }
                        catch (Exception exception)
                        {
                            StartupLog.Write("activation-deferred", exception);
                        }
                    });
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
        catch (Exception exception)
        {
            StartupLog.Write("activation-deferred", exception);
        }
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
            // Startup outlasted the wait: do not drop the jump token. Re-run the jump
            // handling once startup completes (or show whatever startup produced).
            var deferredToken = token;
            AttachStartupReadyContinuationOnce(
                "jump:" + deferredToken,
                ready =>
                {
                    if (ready)
                    {
                        TryHandleJumpActivation(deferredToken);
                    }
                    else
                    {
                        ShowExpanded();
                    }
                });
            return;
        }

        TryHandleJumpActivation(token);
    }

    private void OnNotificationActivated(ActivationRequest request) =>
        Enqueue(() => AsyncFaults.FireAndForget("route-notification-activation", () => RouteNotificationActivationAsync(request)));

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

        if (!request.Confirmed)
        {
            // A plain banner is a hint, not a confirmed navigation. Open Now and keep the
            // vehicle when the packer knew it; never synthesize a destination.
            ShowExpanded();
            SelectNotificationVehicle(request.VehicleId, request.VehicleReference);
            window?.OpenSurface(ViewSurface.Now);
            return;
        }

        if (request.QuickAction is NotificationQuickAction.Lock
            or NotificationQuickAction.Unlock
            or NotificationQuickAction.StartClimate
            or NotificationQuickAction.ResumeChargeSchedule
            or NotificationQuickAction.Mute)
        {
            if (!TryResolveNotificationVehicle(request, out var quickScope))
            {
                window?.ShowFailureNotice(
                    Identifier("notification-quick-action", "notification quick action"),
                    Localized("NotificationQuickActionNoVehicle",
                        "That notification's car is no longer available. Nothing was sent."));
                return;
            }

            if (request.QuickAction == NotificationQuickAction.Mute)
            {
                SetNotificationMuted(quickScope.Vin, true);
                return;
            }

            ShowExpanded();
            RequestNotificationQuickAction(request, quickScope);
            return;
        }

        ShowExpanded();
        if (ViewNavigation.TryParseDeepLink(request.DeepLink, out var surface, out _))
        {
            SelectNotificationVehicle(request.VehicleId, request.VehicleReference);
            window?.OpenSurface(surface);
            return;
        }

        window?.OpenSurface(ViewSurface.Now);
        window?.ShowFailureNotice(
            Identifier("notification-activation", "notification activation"), Localized(
            "NotificationActivationFallback",
            "This notification could not be opened at its destination. Hisingen opened Now instead."));
    }

    /// <summary>
    /// Preserves the vehicle a confirmed or hint notification was filed against. A cold start
    /// carries only the opaque reference, which is resolved against the current fleet; the VIN
    /// never enters shell storage or the notification arguments.
    /// </summary>
    private void SelectNotificationVehicle(string? vin, string? vehicleReference)
    {
        if (providers?.Fleet is not { } fleet)
        {
            return;
        }

        var vehicle = fleet.VisibleVehicles.FirstOrDefault(candidate =>
            (!string.IsNullOrWhiteSpace(vin)
                && string.Equals(candidate.Scope?.Vin, vin, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(vehicleReference)
                && NotificationVehicleReference.Matches(vehicleReference, candidate.Scope?.Vin)));
        if (vehicle.Scope is not null)
        {
            SwitchCar(CarId(vehicle));
        }
    }

    /// <summary>
    /// Resolves a quick action's opaque reference (or the optional VIN carried in-process) and
    /// selects that car before a command is dispatched. A reference that no longer names a visible
    /// car returns false, so the caller refuses rather than falling through to another vehicle.
    /// </summary>
    private bool TryResolveNotificationVehicle(
        ActivationRequest request, out TripHistoryScope scope)
    {
        scope = null!;
        if (providers?.Fleet is not { } fleet)
        {
            return false;
        }

        var vehicle = fleet.VisibleVehicles.FirstOrDefault(candidate =>
            (!string.IsNullOrWhiteSpace(request.VehicleId)
                && string.Equals(candidate.Scope?.Vin, request.VehicleId, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(request.VehicleReference)
                && NotificationVehicleReference.Matches(
                    request.VehicleReference, candidate.Scope?.Vin)));
        if (vehicle.Scope is not { } resolved)
        {
            return false;
        }

        scope = resolved;
        if (session?.SelectedScope() != resolved)
        {
            SwitchCar(CarId(vehicle));
        }

        return session?.SelectedScope() == resolved;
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

    private static bool TryNavigationUri(
        AppActivationArguments activation, out string action, out Uri? link)
    {
        action = string.Empty;
        link = null;
        return activation.Data is Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs protocol
            && protocol.Uri is { } candidate
            && PackagedProtocolActivation.TryParseNavigation(
                new Uri(candidate.AbsoluteUri, UriKind.Absolute), out action, out link);
    }

    private static bool TryCommandUri(
        AppActivationArguments activation, out CommandDeepLinkCommand command)
    {
        command = default;
        return activation.Data is Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs protocol
            && protocol.Uri is { } candidate
            && CommandDeepLinkParser.TryParse(
                new Uri(candidate.AbsoluteUri, UriKind.Absolute), out command);
    }

    private static bool TryShellUri(AppActivationArguments activation, out ShellDeepLink link)
    {
        link = null!;
        return activation.Data is Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs protocol
            && protocol.Uri is { } candidate
            && ShellDeepLinkParser.TryParse(
                new Uri(candidate.AbsoluteUri, UriKind.Absolute), out link);
    }

    /// <summary>Navigation links are data, not commands: they may open a surface or refresh, and
    /// nothing here reaches the command authority.</summary>
    private async Task HandleNavigationLinkAsync(string action, Uri? link)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            if (!await startupReady.Task.WaitAsync(timeout.Token))
            {
                ShowNavigationLinkFailure();
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // Startup outlasted the wait: do not drop the link. Handle it once startup
            // completes, or report the failure if startup itself failed.
            var deferredAction = action;
            var deferredLink = link;
            AttachStartupReadyContinuationOnce(
                "navigation:" + deferredAction + ":" + deferredLink,
                ready =>
                {
                    if (ready)
                    {
                        HandleNavigationLinkWhenReady(deferredAction, deferredLink);
                    }
                    else
                    {
                        ShowNavigationLinkFailure();
                    }
                });
            return;
        }

        HandleNavigationLinkWhenReady(action, link);
    }

    /// <summary>The navigation handling that runs only once startup has completed.</summary>
    private void HandleNavigationLinkWhenReady(string action, Uri? link)
    {
        if (!OAuthProtocolRegistration.HasPackagedIdentity()
            || protocolRegistration?.IsRegistered != true)
        {
            ShowNavigationLinkFailure();
            return;
        }

        ShowExpanded();
        switch (action)
        {
            case "refresh":
                OnRefreshRequested();
                break;
            case "plan":
                window?.OpenSurface(ViewSurface.Plan);
                break;
            case "log":
                window?.OpenSurface(ViewSurface.Log);
                if (link is not null)
                {
                    window?.OpenLogDeepLink(link);
                }

                break;
            case "car":
                window?.OpenSurface(ViewSurface.Car);
                break;
            case "settings":
                window?.OpenSettings();
                break;
            default:
                window?.OpenSurface(ViewSurface.Now);
                break;
        }
    }

    private void ShowNavigationLinkFailure() =>
        window?.ShowFailureNotice(
            Identifier("protocol-activation", "protocol activation"), Localized(
            "ProtocolNavigationUnavailable",
            "That Hisingen link could not be opened. Open Hisingen and try again."));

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
            // Startup outlasted the wait: do not drop the sign-in callback. Handle it
            // once startup completes, or report the failure if startup itself failed.
            var deferredCallback = callback;
            AttachStartupReadyContinuationOnce(
                "protocol:" + deferredCallback,
                deferredReady =>
                {
                    if (deferredReady)
                    {
                        AsyncFaults.FireAndForget("handle-protocol-activation-when-ready", () => HandleProtocolActivationWhenReadyAsync(deferredCallback));
                    }
                    else
                    {
                        ShowProtocolActivationFailure();
                    }
                });
            return;
        }

        if (!ready)
        {
            ShowProtocolActivationFailure();
            return;
        }

        await HandleProtocolActivationWhenReadyAsync(callback);
    }

    /// <summary>The protocol handling that runs only once startup has completed.</summary>
    private async Task HandleProtocolActivationWhenReadyAsync(Uri callback)
    {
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
                    // A refresh carries no destination, but a connected reader stranded on
                    // Welcome still lands on the shell; otherwise it keeps its surface.
                    window?.ExitWelcomeOnboardingToSignedInShell();
                    OnRefreshRequested();
                    break;
                case JumpListTokens.JumpAction.Now:
                    ShowExpanded();
                    window?.OpenSurface(ViewSurface.Now);
                    break;
                case JumpListTokens.JumpAction.Plan:
                    ShowExpanded();
                    window?.OpenSurface(ViewSurface.Plan);
                    break;
                case JumpListTokens.JumpAction.Log:
                    ShowExpanded();
                    window?.OpenSurface(ViewSurface.Log);
                    break;
                case JumpListTokens.JumpAction.CarPage:
                    ShowExpanded();
                    window?.OpenSurface(ViewSurface.Car);
                    break;
                case JumpListTokens.JumpAction.Settings:
                    ShowExpanded();
                    window?.OpenSettings();
                    break;
                case JumpListTokens.JumpAction.SwitchCar:
                    var vehicles = providers?.Fleet.VisibleVehicles;
                    if (vehicles is { } cars && jump.CarIndex is >= 0 && jump.CarIndex < cars.Count)
                    {
                        ShowExpanded();
                        SwitchCar(CarId(cars[jump.CarIndex]));
                        window?.ExitWelcomeOnboardingToSignedInShell();
                    }

                    break;
            }
        });

        return true;
    }

    private void RefreshJumpList()
    {
        var vehicles = providers?.Fleet.VisibleVehicles ?? [];
        // P3-36: the main pages are the Windows stand-in for Spotlight/Shortcuts. Cars follow,
        // indexed so the shell never stores provider, account or VIN text.
        var tasks = new List<JumpListService.JumpListTask>
        {
            new(Localized("Settings.Hotkeys.Action.Refresh", "Refresh"), JumpListTokens.RefreshToken),
            new(Localized("Settings.Hotkeys.Action.Now", "Now"), JumpListTokens.NowToken),
            new(Localized("Settings.Hotkeys.Action.Plan", "Plan"), JumpListTokens.PlanToken),
            new(Localized("Settings.Hotkeys.Action.Log", "Log"), JumpListTokens.LogToken),
            new(Localized("Settings.Hotkeys.Action.Car", "Car"), JumpListTokens.CarPageToken),
            new(Localized("Settings.Hotkeys.Action.Settings", "Settings"), JumpListTokens.SettingsToken)
        };
        for (var index = 0; index < vehicles.Count && tasks.Count < 12; index++)
        {
            var vehicle = vehicles[index];
            tasks.Add(new JumpListService.JumpListTask(
                VehicleDisplayName(vehicle, forJumpList: true), JumpListTokens.CarToken(index)));
        }

        JumpListService.Refresh(tasks);
    }
}
