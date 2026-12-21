using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Trips;

namespace Hisingen.App;

public sealed partial class App
{
    /// <summary>
    /// Routes every macOS-style <c>hisingen://</c> link. Navigation is data; a command still goes
    /// through <see cref="MainWindow.RequestRemoteCommand"/>, the shared authority, router,
    /// verifier and provider sink. The scheme belongs to the MSIX manifest: the standalone EXE
    /// registers nothing, so it refuses an activation explicitly instead of pretending support.
    /// </summary>
    private async Task HandleShellLinkAsync(ShellDeepLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            if (!await startupReady.Task.WaitAsync(timeout.Token))
            {
                ShowShellLinkFailure();
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // Startup outlasted the wait: do not drop the link. Handle it once startup
            // completes, or report the failure if startup itself failed.
            var deferredLink = link;
            AttachStartupReadyContinuationOnce(
                ShellLinkContinuationKey(deferredLink),
                ready =>
                {
                    if (ready)
                    {
                        HandleShellLinkWhenReady(deferredLink);
                    }
                    else
                    {
                        ShowShellLinkFailure();
                    }
                });
            return;
        }

        HandleShellLinkWhenReady(link);
    }

    /// <summary>The shell-link handling that runs only once startup has completed.</summary>
    private void HandleShellLinkWhenReady(ShellDeepLink link)
    {
        if (!OAuthProtocolRegistration.HasPackagedIdentity()
            || protocolRegistration?.IsRegistered != true)
        {
            ShowPackagedLinkFailure();
            return;
        }

        ShowExpanded();
        switch (link.Action)
        {
            case ShellDeepLinkAction.SelectCar:
                if (!SelectLinkedVehicle(link.Vin, link.VehicleIndex))
                {
                    ShowShellLinkFailure();
                }

                break;
            case ShellDeepLinkAction.Refresh:
                OnRefreshRequested();
                break;
            case ShellDeepLinkAction.Settings:
                window?.OpenSettings();
                break;
            case ShellDeepLinkAction.ToggleSettings:
                window?.ToggleSettings();
                break;
            case ShellDeepLinkAction.Status:
                window?.OpenSurface(ViewSurface.Now);
                break;
            case ShellDeepLinkAction.Command:
                RequestShellCommand(link);
                break;
            default:
                ShowShellLinkFailure();
                break;
        }
    }

    /// <summary>
    /// The coalescing key for a deferred shell link: identical links share one continuation,
    /// while any field that changes the handling produces a distinct key.
    /// </summary>
    internal static string ShellLinkContinuationKey(ShellDeepLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        var timerKey = link.Timer is not { } timer
            ? string.Empty
            : FormattableString.Invariant(
                $"{timer.StartHour}:{timer.StopHour}:{timer.Active}:{(timer.Weekdays is null ? string.Empty : string.Join(",", timer.Weekdays))}");
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"shell:{link.Action}:{link.Command}:{link.Vin}:{link.VehicleIndex}:{link.TemperatureCelsius}:{link.Amperes}:{link.Percent}:{link.DelayMinutes}:{link.RuntimeMinutes}:{timerKey}:{link.Id}:{link.Alias}:{link.Enabled}");
    }

    private void RequestShellCommand(ShellDeepLink link)
    {
        // A target VIN is resolved against the visible fleet first; an unknown VIN selects nothing
        // and sends nothing. The command then uses the selected car's scope, never the raw URL text.
        if (!string.IsNullOrWhiteSpace(link.Vin) && !SelectLinkedVehicle(link.Vin, null))
        {
            ShowCommandLinkFailure();
            return;
        }

        if (session?.SelectedScope() is not { } scope)
        {
            ShowCommandLinkFailure();
            return;
        }

        if (!CommandDeepLinkMapping.TryMap(link, DefaultClimateTemperature, out var mapped))
        {
            ShowCommandLinkFailure();
            return;
        }

        window?.RequestRemoteCommand(new NowCommandRequest(
            mapped.Control, mapped.Command, mapped.Parameters,
            RequiresValue: false, VehicleId: CarId(scope),
            RequiresConfirmation: true));
    }

    /// <summary>
    /// Selects a car from a link by VIN or by its index in the visible fleet. A switch schedules
    /// a refresh through the one selection path; the return value says whether the car is now
    /// selected, so a command link cannot fall through to a different car.
    /// </summary>
    private bool SelectLinkedVehicle(string? vin, int? index)
    {
        var vehicles = providers?.Fleet.VisibleVehicles ?? [];
        Hisingen.Persistence.Refresh.FleetVehicle? target = null;
        if (!string.IsNullOrWhiteSpace(vin))
        {
            target = vehicles.FirstOrDefault(vehicle => string.Equals(
                vehicle.Scope?.Vin, vin, StringComparison.OrdinalIgnoreCase));
        }
        else if (index is int position && position >= 0 && position < vehicles.Count)
        {
            target = vehicles[position];
        }

        if (target is not { Scope: { } scope })
        {
            return false;
        }

        if (providers?.Fleet.Selected is { } selected
            && string.Equals(CarId(selected), CarId(scope), StringComparison.Ordinal))
        {
            return true;
        }

        SwitchCar(CarId(scope));
        return providers?.Fleet.Selected is { } current
            && string.Equals(CarId(current), CarId(scope), StringComparison.Ordinal);
    }

    /// <summary>
    /// A quick action is a confirmed user gesture, but it still uses the same command request,
    /// router, verifier, provider sink and one-at-a-time gate as a Now card. Mute never reaches the
    /// command path; the caller applies it to the local preference instead.
    /// </summary>
    private void RequestNotificationQuickAction(
        ActivationRequest request, TripHistoryScope scope)
    {
        if (NotificationActionCommand.For(request.QuickAction) is not { } command)
        {
            return;
        }

        var control = request.QuickAction switch
        {
            NotificationQuickAction.Lock or NotificationQuickAction.Unlock => NowQuickControl.Locks,
            NotificationQuickAction.StartClimate => NowQuickControl.Climate,
            NotificationQuickAction.ResumeChargeSchedule => NowQuickControl.Charging,
            _ => NowQuickControl.Locks
        };
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        if (command == CommandCase.StartClimate)
        {
            parameters["temperature"] = DefaultClimateTemperature
                .ToString("0.#", CultureInfo.InvariantCulture);
        }

        window?.RequestRemoteCommand(new NowCommandRequest(
            control, command, parameters, RequiresValue: false, VehicleId: CarId(scope)));
    }

    private double DefaultClimateTemperature =>
        TryGetPreference(PreferenceKeys.RemoteClimateTemperature, PreferenceKeys.RemoteClimateTemperature.Default);

    /// <summary>
    /// The palette's seven remote rows, each answered by the same <see cref="CommandRouter"/>
    /// availability query the Car and tray controls use. The reason is the authority's own, so a
    /// disabled row and a refused send cannot disagree.
    /// </summary>
    internal IReadOnlyList<CommandPaletteRemoteCommand> BuildCommandPaletteRemoteCommands()
    {
        var unavailable = commandRouter is null || ownerVerifier is null || commandSink is null
            ? Localized("QuickControlUnavailable",
                "Remote commands aren't connected in this session. Nothing was sent.")
            : session?.SelectedScope() is null
                ? Localized("QuickControlNoCar", "Select a car first. Nothing was sent.")
                : null;
        var climate = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["temperature"] = DefaultClimateTemperature.ToString("0.#", CultureInfo.InvariantCulture)
        };

        string? Reason(CommandCase command)
        {
            if (unavailable is not null)
            {
                return unavailable;
            }

            var scope = session?.SelectedScope();
            if (scope is null || commandRouter is not { } router || commandSink is not { } sink
                || CommandFeature.For(command) is not { } feature)
            {
                return Localized("QuickControlCapability",
                    "This car or account does not allow this command. Nothing was sent.");
            }

            try
            {
                if (!sink.Supports(command, scope))
                {
                    return Localized("QuickControlProviderUnavailable",
                        "The selected car service cannot send this command in this build. Nothing will be sent.");
                }

                var parameters = command == CommandCase.StartClimate
                    ? climate
                    : new Dictionary<string, string>(StringComparer.Ordinal);
                var request = new CommandRequest(
                    command, scope, parameters, AppFeatures.Id(feature), command.ToString(),
                    RequiresConfirmation: false);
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
                StartupLog.Write("palette-command-availability", exception);
                return Localized("QuickControlUnavailable",
                    "Remote commands aren't connected in this session. Nothing was sent.");
            }
        }

        return CommandPaletteCommands.Build(unavailable, Reason, climate);
    }

    private void ShowShellLinkFailure() =>
        window?.ShowFailureNotice(
            Identifier("protocol-link", "protocol link"),
            Localized("ProtocolLinkUnavailable",
                "That Hisingen link isn't available. Open Hisingen and try again."));

    private void ShowCommandLinkFailure() =>
        window?.ShowFailureNotice(
            Identifier("protocol-command", "protocol command"),
            Localized("ProtocolCommandUnavailable",
                "That command isn't available for the selected car. Nothing was sent."));

    private void ShowPackagedLinkFailure() =>
        window?.ShowFailureNotice(
            Identifier("protocol-packaged", "protocol package"),
            Localized("ProtocolPackagedOnly",
                "This link needs the installed Hisingen package. The standalone app does not register hisingen:// links."));
}
