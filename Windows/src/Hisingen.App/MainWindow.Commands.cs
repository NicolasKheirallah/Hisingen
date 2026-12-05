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
    internal void RequestQuickControl(NowCommandRequest request)
    {
        if (lastNowSnapshot is { } snapshot && snapshot.SelectedCarId == request.VehicleId
            && snapshot.CommandIntents?.GetValueOrDefault(request.Control) is { } current
            && current.Command == request.Command && current.Parameters.Count == request.Parameters.Count
            && request.Parameters.All(pair => current.Parameters.GetValueOrDefault(pair.Key) == pair.Value))
        {
            OnCommandRequested(this, request);
            return;
        }

        ShowControlReceipt(request.Control, Localized("QuickControlCapability",
            "This car or account does not allow this command. Nothing was sent."));
    }

    /// <summary>
    /// Preferred quick-control path. A value the reader still has to choose is never guessed; every
    /// other intent goes through the same authority, verifier and sink as the tray and CLI.
    /// </summary>
    private async void OnCommandRequested(object? sender, NowCommandRequest request)
    {
        if (request.RequiresValue)
        {
            ShowControlReceipt(request.Control, Localized("QuickControlNeedsValue",
                "Choose the setting in Car first. Nothing was sent."));
            return;
        }

        if (commandRouter is null || ownerVerifier is null || commandSink is null || session is null)
        {
            ShowControlReceipt(request.Control, Localized("QuickControlUnavailable",
                "Remote commands aren't connected in this session. Nothing was sent."));
            return;
        }

        var scope = session.SelectedScope();
        if (scope is null || request.VehicleId != VehicleId(scope))
        {
            ShowControlReceipt(request.Control, Localized("QuickControlNoCar",
                "Select a car first. Nothing was sent."));
            return;
        }

        var commandRequest = new CommandRequest(
            request.Command, scope,
            new Dictionary<string, string>(request.Parameters, StringComparer.Ordinal),
            AppFeatures.Id(request.Control switch
            {
                NowQuickControl.Climate => AppFeature.RemoteClimate,
                NowQuickControl.AirCleaning => AppFeature.RemotePreCleaning,
                NowQuickControl.Charging or NowQuickControl.ChargeLimit or NowQuickControl.CurrentLimit
                    => AppFeature.RemoteCharging,
                NowQuickControl.Windows => AppFeature.RemoteWindows,
                NowQuickControl.Locate => AppFeature.RemoteHonkFlash,
                _ => AppFeature.RemoteLocks
            }), request.Command.ToString(),
            RequiresConfirmation: false);
        if (!commandDispatchGate.Wait(0))
        {
            ShowControlReceipt(request.Control, Localized(
                "QuickControlAlreadyPending",
                "Another vehicle command is still pending. Check its status before trying again."));
            return;
        }

        var sink = new DeliveryRecordingSink(commandSink);
        SetControlSending(request.Control, true);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var result = await commandRouter.DispatchAsync(
                commandRequest, ownerVerifier, sink, cancellationToken: timeout.Token);
            CommandCompleted?.Invoke(scope, result, commandRequest);
            StartupLog.Write("command", new InvalidOperationException(
                $"command {request.Command} -> {result.Status}"));
            if (session?.SelectedScope() == scope)
            {
                ShowControlReceipt(request.Control, MessageFor(request.Command, result, sink.LastError));
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("command", exception);
            if (session?.SelectedScope() == scope)
            {
                ShowControlReceipt(request.Control, Localized("QuickControlFailed",
                    "Hisingen could not send this. Nothing is confirmed."));
            }
        }
        finally
        {
            SetControlSending(request.Control, false);
            commandDispatchGate.Release();
        }
    }

    private static string VehicleId(TripHistoryScope scope) =>
        string.Join((char)31, scope.Provider, scope.AccountId, scope.Vin);

    private async void OnNowLimitEditRequested(object? sender, NowQuickControl control)
    {
        if (lastNowSnapshot is not { SelectedCarId: { } vehicleId } snapshot
            || snapshot.CommandIntents?.GetValueOrDefault(control) is not { NumericRange: { } limits } request)
        {
            return;
        }

        var target = control == NowQuickControl.ChargeLimit;
        var label = target ? Localized("NowControlChargeLimit.Text", "Charge limit")
            : Localized("NowControlCurrentLimit.Text", "Current limit");
        var field = new TextBox
        {
            Header = target ? $"{label} ({limits.Lower}–{limits.Upper}%)" : $"{label} ({limits.Lower}–{limits.Upper} A)",
            InputScope = new InputScope
            {
                Names = { new InputScopeName { NameValue = InputScopeNameValue.Number } }
            }
        };
        var dialog = new ContentDialog
        {
            XamlRoot = RootPanel.XamlRoot,
            Title = label,
            Content = field,
            PrimaryButtonText = Localized("Save", "Save"),
            CloseButtonText = Localized("Cancel", "Cancel"),
            IsPrimaryButtonEnabled = false
        };
        field.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = LimitStepping.Entry(field.Text, limits) is not null;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && LimitStepping.Entry(field.Text, limits) is { } value)
            {
                OnCommandRequested(this, request with
                {
                    VehicleId = vehicleId,
                    Parameters = new Dictionary<string, string>
                    {
                        [target ? "percent" : "amps"] = value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    }
                });
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("now-limit-entry", exception);
        }
    }

    /// <summary>
    /// BUG-31: a tap's real outcome is both kept on its control and announced in the shell notice.
    /// Nothing is marked sent unless the authority actually admitted and delivered it.
    /// </summary>
    private void ShowControlReceipt(NowQuickControl control, string text) =>
        ShowControlReceipt(control, new CommandMessage(text));

    private void ShowControlReceipt(NowQuickControl control, CommandMessage message)
    {
        controlReceipts[control] = message;
        ShowCommandNotice(message);
        if (FindPage<NowPage>() is { } now && lastNowSnapshot is { } current)
        {
            ApplyNow(now, current);
        }
    }

    private void ShowCommandNotice(CommandMessage? message)
    {
        noticeMessage = message;
        try
        {
            CommandNoticeText.Text = message?.Text ?? string.Empty;
            CommandNotice.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception exception)
        {
            StartupLog.Write("command-notice", exception);
        }
    }

    private CommandMessage MessageFor(CommandCase command, CommandResult result, string? providerError)
    {
        var observable = CommandObservation.CanObserve(command);
        var text = result.Status == CommandStatus.Delivered && !observable
            ? Localized("QuickControlAccepted",
                "The car service accepted this. Hisingen cannot confirm it from the car.")
            : ReceiptWords(result.Status, providerError);
        return observable && result.Status is CommandStatus.Delivered or CommandStatus.UnknownOutcome
            ? new CommandMessage(text, result.ReceiptId, result.Status == CommandStatus.Delivered)
            : new CommandMessage(text);
    }

    /// <summary>
    /// A confirmed send needs no message. One whose window closed stops saying "not yet"; an
    /// uncertain send keeps its own warning.
    /// </summary>
    private CommandMessage? Settled(CommandMessage message) =>
        message.ReceiptId is not { } id ? message : SettlementOf?.Invoke(id) switch
        {
            CommandSettlement.Confirmed => null,
            CommandSettlement.Unconfirmed when message.AwaitsProof => new CommandMessage(
                Localized("QuickControlNotConfirmed",
                    "The car did not confirm this. Check the car before sending it again.")),
            _ => message
        };

    private void SettleCommandMessages()
    {
        foreach (var (control, message) in controlReceipts.ToArray())
        {
            if (Settled(message) is not { } next)
            {
                controlReceipts.Remove(control);
            }
            else
            {
                controlReceipts[control] = next;
            }
        }

        if (noticeMessage is { } shown && Settled(shown) is var settled && settled != shown)
        {
            ShowCommandNotice(settled);
        }
    }

    // The reason the Volvo and Polestar sinks give while no vendor command transport exists.
    private const string VendorTransportUnavailable = "command_transport_unavailable";

    /// <summary>What a command outcome means for the reader. Refusals say why, in words.</summary>
    private string ReceiptWords(CommandStatus status, string? providerError) => status switch
    {
        CommandStatus.UnknownOutcome => Localized("QuickControlUnknown",
            "The command may have reached the car. Check the car before sending it again."),
        CommandStatus.TransportFailed
            when providerError?.StartsWith("rejected:", StringComparison.Ordinal) == true =>
            providerError["rejected:".Length..],
        CommandStatus.Delivered => Localized("QuickControlSent",
            "Sent to the car. It has not confirmed yet."),
        CommandStatus.Observed => Localized("QuickControlConfirmed",
            "Confirmed by the car."),
        CommandStatus.DeniedOptIn => Localized("QuickControlOptIn",
            "Remote commands are off for this feature. Turn them on in Settings. Nothing was sent."),
        CommandStatus.DeniedCapability => Localized("QuickControlCapability",
            "This car or account does not allow this command. Nothing was sent."),
        CommandStatus.DeniedScope => Localized("QuickControlScope",
            "This command is for a different car than the one selected. Nothing was sent."),
        CommandStatus.DeniedParameters => Localized("QuickControlParameters",
            "This command is missing a value. Nothing was sent."),
        CommandStatus.DeniedCooldown => Localized("QuickControlCooldown",
            "Wait a moment before sending this again. Nothing was sent."),
        CommandStatus.DeniedConfirmation => Localized("QuickControlConfirmation",
            "Owner confirmation was not completed. Nothing was sent."),
        CommandStatus.Cancelled => Localized("QuickControlCancelled",
            "Cancelled. Nothing was sent."),
        CommandStatus.TimedOut => Localized("QuickControlTimedOut",
            "Timed out before the car answered. Check the Log before sending again."),
        CommandStatus.TransportFailed when providerError == VendorTransportUnavailable =>
            Localized("QuickControlNoVendorService",
                "The car maker's command service is not connected in this build, so nothing was sent."),
        _ => Localized("QuickControlRefused",
            "The car service refused this command. Nothing was confirmed."),
    };

    /// <summary>Passes a command to the real sink and keeps the provider's refusal reason for the tile.</summary>
    private sealed class DeliveryRecordingSink(IProviderCommandSink inner) : IProviderCommandSink
    {
        public string? LastError { get; private set; }

        public bool Supports(CommandCase command, TripHistoryScope scope) =>
            inner.Supports(command, scope);

        public async Task<ProviderDelivery> SendAsync(
            CommandCase command, TripHistoryScope scope,
            IReadOnlyDictionary<string, string> parameters, CredentialGrant grant,
            CancellationToken cancellationToken)
        {
            var delivery = await inner.SendAsync(command, scope, parameters, grant, cancellationToken)
                .ConfigureAwait(false);
            LastError = delivery.Error;
            return delivery;
        }
    }
}
