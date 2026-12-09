using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;

namespace Hisingen.App;

public sealed partial class App
{
    /// <summary>
    /// P1-12: a command link can only replay one of the intents the current projection already
    /// offered. Scope, consent, capability and confirmation stay with the shared command path.
    /// </summary>
    private async Task HandleCommandLinkAsync(CommandDeepLinkCommand command)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            if (!await startupReady.Task.WaitAsync(timeout.Token))
            {
                ShowCommandLinkFailure();
                return;
            }
        }
        catch (OperationCanceledException)
        {
            ShowCommandLinkFailure();
            return;
        }

        if (!OAuthProtocolRegistration.HasPackagedIdentity()
            || protocolRegistration?.IsRegistered != true)
        {
            ShowCommandLinkFailure();
            return;
        }

        ShowExpanded();
        var now = lastSnapshot?.Now;
        var target = MapCommand(command);
        if (now is not { SelectedCarId: { Length: > 0 } vehicleId }
            || target is not { } mapped
            || now.CommandIntents?.GetValueOrDefault(mapped.Control) is not { } intent
            || intent.Command != mapped.Command)
        {
            ShowCommandLinkFailure();
            return;
        }

        window?.RequestQuickControl(intent with { VehicleId = vehicleId });
    }

    private static (NowQuickControl Control, CommandCase Command)? MapCommand(
        CommandDeepLinkCommand command) => command switch
        {
            CommandDeepLinkCommand.Lock => (NowQuickControl.Locks, CommandCase.Lock),
            CommandDeepLinkCommand.Unlock => (NowQuickControl.Locks, CommandCase.Unlock),
            CommandDeepLinkCommand.StartClimate => (NowQuickControl.Climate, CommandCase.StartClimate),
            CommandDeepLinkCommand.StopClimate => (NowQuickControl.Climate, CommandCase.StopClimate),
            CommandDeepLinkCommand.StartPreCleaning => (NowQuickControl.AirCleaning, CommandCase.StartPreCleaning),
            CommandDeepLinkCommand.StopPreCleaning => (NowQuickControl.AirCleaning, CommandCase.StopPreCleaning),
            CommandDeepLinkCommand.StartCharging => (NowQuickControl.Charging, CommandCase.StartChargingOverride),
            CommandDeepLinkCommand.StopCharging => (NowQuickControl.Charging, CommandCase.StopChargingOverride),
            CommandDeepLinkCommand.OpenWindows => (NowQuickControl.Windows, CommandCase.OpenWindows),
            CommandDeepLinkCommand.CloseWindows => (NowQuickControl.Windows, CommandCase.CloseWindows),
            CommandDeepLinkCommand.FlashLights => (NowQuickControl.Locate, CommandCase.FlashLights),
            CommandDeepLinkCommand.HonkAndFlash => (NowQuickControl.Locate, CommandCase.HonkAndFlash),
            _ => null
        };

    private void ShowCommandLinkFailure() =>
        window?.ShowFailureNotice(
            Identifier("protocol-command", "protocol command"),
            Localized(
                "ProtocolCommandUnavailable",
                "That command isn't available for the selected car. Nothing was sent."));
}
