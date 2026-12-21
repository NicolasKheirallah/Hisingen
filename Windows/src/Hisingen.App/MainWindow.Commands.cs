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
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? commandNoticeTimer;
    private DateTimeOffset controlReceiptShownAt = DateTimeOffset.MinValue;

    /// <summary>
    /// Routes a Plan command edit through the same authority as Now, the tray and the CLI. The
    /// Plan surface names the command; its own permission, capability, values and confirmation
    /// are checked by the authority before anything reaches the car.
    /// </summary>
    private async void OnPlanChargingCommandRequested(object? sender, PlanChargingRequest request)
    {
        try
        {
            await OnPlanChargingCommandRequestedCoreAsync(sender, request);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-plan-charging-command-requested", exception,
                () => ShowFailureNotice("on-plan-charging-command-requested", Localized("AsyncActionFailed", "That did not finish. Check the car's status before trying again. Details are in the log.")));
        }
    }

    private async Task OnPlanChargingCommandRequestedCoreAsync(object? sender, PlanChargingRequest request)
    {
        var plan = sender as PlanPage ?? FindPage<PlanPage>();
        if (plan is null)
        {
            return;
        }

        if (session?.SelectedScope() is not { } scope)
        {
            plan.ApplyCommandFeedback(Localized("QuickControlNoCar",
                "Select a car first. Nothing was sent."), false);
            return;
        }

        if (commandRouter is null || ownerVerifier is null || commandSink is null)
        {
            plan.ApplyCommandFeedback(Localized("QuickControlUnavailable",
                "Remote commands aren't connected in this session. Nothing was sent."), false);
            return;
        }

        if (!commandDispatchGate.Wait(0))
        {
            plan.ApplyCommandFeedback(Localized("QuickControlAlreadyPending",
                "Another vehicle command is still pending. Check its status before trying again."), false);
            return;
        }

        try
        {
            var sink = new DeliveryRecordingSink(commandSink);
            var commandRequest = new CommandRequest(
                request.Command,
                scope,
                new Dictionary<string, string>(request.Parameters, StringComparer.Ordinal),
                PlanCommandFeature(request.Command),
                request.Command.ToString(),
                RequiresConfirmation: false,
                PreviousChargeTarget: PreviousChargeTargetFor(request.Command));
            plan.SetCommandSending(request.Command);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var result = await commandRouter.DispatchAsync(
                commandRequest, ownerVerifier, sink, cancellationToken: timeout.Token);
            CommandCompleted?.Invoke(scope, result, commandRequest);
            if (result.Status is not (CommandStatus.Delivered or CommandStatus.Observed))
            {
                StartupLog.Write("plan-command", new InvalidOperationException(
                    $"command {request.Command} -> {result.Status}"));
            }
            else
            {
                StartupLog.Info("plan-command", $"command {request.Command} -> {result.Status}");
            }
            if (session?.SelectedScope() == scope)
            {
                var message = MessageFor(request.Command, result, sink.LastError, sink.LastStage);
                plan.ApplyCommandFeedback(message.Text,
                    result.Status is CommandStatus.Delivered or CommandStatus.Observed);
                ShowCommandNotice(message);
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-command", exception);
            if (session?.SelectedScope() == scope)
            {
                plan.ApplyCommandFeedback(Localized("QuickControlFailed",
                    "Hisingen could not send this. Nothing is confirmed."), false);
            }
        }
        finally
        {
            commandDispatchGate.Release();
        }
    }

    private static string PlanCommandFeature(CommandCase command) => AppFeatures.Id(command switch
    {
        CommandCase.StartEngine or CommandCase.StopEngine => AppFeature.RemoteClimate,
        CommandCase.LockReducedGuard => AppFeature.RemoteLocks,
        CommandCase.ScheduleOta or CommandCase.InstallOtaNow or CommandCase.CancelOta
            => AppFeature.RemoteOta,
        _ => AppFeature.RemoteCharging
    });

    /// <summary>
    /// A charge-target undo needs the value the car held before this dispatch. The last Now
    /// snapshot is the source of that answer; without it the authority offers no target undo
    /// rather than guessing a previous percentage.
    /// </summary>
    private int? PreviousChargeTargetFor(CommandCase command) =>
        command == CommandCase.SetChargeTarget ? lastNowSnapshot?.ChargeTargetPercentage : null;

    /// <summary>Re-sends a receipt only when its command and values are known without guessing.</summary>
    private void RetryReceipt(CommandReceiptViewModel receipt)
    {
        if (receipt.Command is not { } command || session?.SelectedScope() is not { } scope)
        {
            return;
        }

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        if (command == CommandCase.SetChargeTarget && receipt.RequestedValue is { } percent)
        {
            parameters["percent"] = percent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (command == CommandCase.SetAmpLimit && receipt.RequestedValue is { } amps)
        {
            parameters["amps"] = amps.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (command is CommandCase.SetChargeTarget or CommandCase.SetAmpLimit)
        {
            ShowCommandNotice(new CommandMessage(Localized("QuickControlRetryNeedsValue",
                "The original value is no longer available. Choose it again in the control.")));
            return;
        }

        var control = command switch
        {
            CommandCase.SetChargeTarget => NowQuickControl.ChargeLimit,
            CommandCase.SetAmpLimit => NowQuickControl.CurrentLimit,
            CommandCase.StartChargingOverride or CommandCase.StopChargingOverride =>
                NowQuickControl.Charging,
            CommandCase.StartClimate or CommandCase.StopClimate
                or CommandCase.StartPreCleaning or CommandCase.StopPreCleaning => NowQuickControl.Climate,
            CommandCase.OpenWindows or CommandCase.CloseWindows => NowQuickControl.Windows,
            CommandCase.OpenTailgate or CommandCase.CloseTailgate => NowQuickControl.Tailgate,
            CommandCase.StartEngine or CommandCase.StopEngine => NowQuickControl.Climate,
            _ => NowQuickControl.Locks
        };
        OnCommandRequested(this, new NowCommandRequest(
            control, command, parameters, RequiresValue: false, VehicleId: VehicleId(scope)));
    }

    private async Task UndoReceiptAsync(string receiptId)
    {
        if (commandRouter is null || ownerVerifier is null || commandSink is null
            || session?.SelectedScope() is not { } scope)
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var transport = new ProviderCommandTransport(scope, commandSink, CredentialGrant.Write);
            var result = await commandRouter.UndoAsync(
                receiptId, ownerVerifier, transport, timeout.Token);
            ShowCommandNotice(new CommandMessage(result.Status switch
            {
                CommandStatus.Delivered or CommandStatus.Observed => Localized(
                    "QuickControlUndone", "The reversal was sent to the car."),
                CommandStatus.UndoExpired => Localized(
                    "QuickControlUndoExpired", "The undo window has closed. Check the car."),
                CommandStatus.DeniedConfirmation => Localized(
                    "QuickControlConfirmation", "Owner confirmation was not completed. Nothing was sent."),
                _ => Localized(
                    "QuickControlUndoFailed", "The reversal could not be confirmed.")
            }));
            if (result.Status is CommandStatus.Delivered or CommandStatus.Observed
                or CommandStatus.UnknownOutcome)
            {
                RefreshRequested?.Invoke();
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("undo-receipt", exception);
            ShowCommandNotice(new CommandMessage(Localized(
                "QuickControlUndoFailed", "The reversal could not be confirmed.")));
        }
    }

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

        ShowControlReceipt(request.Control, NotSent(Localized("QuickControlCapability",
            "This car or account does not allow this command. Nothing was sent.")));
    }

    private CommandMessage NotSent(string text) =>
        new(text, CardText: CardText(CardOutcome.NotSent));

    internal enum CardOutcome
    {
        NotSent,
        NotAccepted
    }

    private string CardText(CardOutcome outcome) => outcome == CardOutcome.NotSent
        ? Localized("NowControlNotSent", "Not sent")
        : Localized("NowControlNotAccepted", "Not accepted");

    /// <summary>The short card form of an outcome, or null when the card shows the sentence.</summary>
    internal static CardOutcome? CardOutcomeOf(CommandStatus status, string? providerError) =>
        status switch
        {
            CommandStatus.DeniedOptIn or CommandStatus.DeniedCapability or CommandStatus.DeniedScope
                or CommandStatus.DeniedParameters or CommandStatus.DeniedCooldown
                or CommandStatus.DeniedConfirmation or CommandStatus.Cancelled =>
                CardOutcome.NotSent,
            CommandStatus.TransportFailed when providerError == VendorTransportUnavailable =>
                CardOutcome.NotSent,
            // A refusal from the service may or may not have reached the car.
            CommandStatus.TransportFailed => CardOutcome.NotAccepted,
            _ => null
        };

    /// <summary>
    /// Preferred quick-control path. A value the reader still has to choose is never guessed; every
    /// other intent goes through the same authority, verifier and sink as the tray and CLI.
    /// </summary>
    private async void OnCommandRequested(object? sender, NowCommandRequest request)
    {
        try
        {
            await DispatchRemoteCommandAsync(request, trackControl: true);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("now-command-requested", exception,
                () => ShowFailureNotice("now-command-requested", Localized("AsyncActionFailed",
                    "That did not finish. Check the car's status before trying again. Details are in the log.")));
        }
    }

    /// <summary>
    /// A command from the palette or a protocol link. It uses the same router, verifier, provider
    /// sink and one-at-a-time gate as a Now tap, but keeps its outcome in the shell notice instead
    /// of painting a control card the command did not come from.
    /// </summary>
    internal void RequestRemoteCommand(NowCommandRequest request) =>
        AsyncFaults.FireAndForget("dispatch-remote-command", () => DispatchRemoteCommandAsync(request, trackControl: false));

    private async Task DispatchRemoteCommandAsync(NowCommandRequest request, bool trackControl)
    {
        void Report(CommandMessage message)
        {
            if (trackControl)
            {
                ShowControlReceipt(request.Control, message);
            }
            else
            {
                ShowCommandNotice(message);
            }
        }

        if (request.RequiresValue)
        {
            Report(NotSent(Localized("QuickControlNeedsValue",
                "Choose the setting in Car first. Nothing was sent.")));
            return;
        }

        if (commandRouter is null || ownerVerifier is null || commandSink is null || session is null)
        {
            Report(NotSent(Localized("QuickControlUnavailable",
                "Remote commands aren't connected in this session. Nothing was sent.")));
            return;
        }

        if (CommandFeature.For(request.Command) is not { } feature)
        {
            Report(NotSent(Localized("QuickControlCapability",
                "This car or account does not allow this command. Nothing was sent.")));
            return;
        }

        var scope = session.SelectedScope();
        if (scope is null || request.VehicleId != VehicleId(scope))
        {
            Report(NotSent(Localized("QuickControlNoCar",
                "Select a car first. Nothing was sent.")));
            return;
        }

        var commandRequest = new CommandRequest(
            request.Command, scope,
            new Dictionary<string, string>(request.Parameters, StringComparer.Ordinal),
            AppFeatures.Id(feature), request.Command.ToString(),
            RequiresConfirmation: request.RequiresConfirmation,
            PreviousChargeTarget: PreviousChargeTargetFor(request.Command));
        if (!commandDispatchGate.Wait(0))
        {
            Report(new CommandMessage(Localized(
                "QuickControlAlreadyPending",
                "Another vehicle command is still pending. Check its status before trying again.")));
            return;
        }

        try
        {
            var sink = new DeliveryRecordingSink(commandSink);
            if (trackControl)
            {
                SetControlSending(request.Control, true);
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var result = await commandRouter.DispatchAsync(
                commandRequest, ownerVerifier, sink, cancellationToken: timeout.Token);
            CommandCompleted?.Invoke(scope, result, commandRequest);
            if (result.Status is not (CommandStatus.Delivered or CommandStatus.Observed))
            {
                StartupLog.Write("command", new InvalidOperationException(
                    $"command {request.Command} -> {result.Status}"));
            }
            else
            {
                StartupLog.Info("command", $"command {request.Command} -> {result.Status}");
            }
            if (session?.SelectedScope() == scope)
            {
                Report(MessageFor(request.Command, result, sink.LastError, sink.LastStage));
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("command", exception);
            if (session?.SelectedScope() == scope)
            {
                Report(new CommandMessage(Localized("QuickControlFailed",
                    "Hisingen could not send this. Nothing is confirmed.")));
            }
        }
        finally
        {
            // Release must not be gated on UI feedback: a throwing SetControlSending(false)
            // (or SetControlSending(true) failing into the catch above) would otherwise leak
            // the one-slot gate and refuse every later vehicle command until restart.
            try
            {
                if (trackControl)
                {
                    SetControlSending(request.Control, false);
                }
            }
            finally
            {
                commandDispatchGate.Release();
            }
        }
    }

    private static string VehicleId(TripHistoryScope scope) =>
        string.Join((char)31, scope.Provider, scope.AccountId, scope.Vin);

    private async void OnNowLimitEditRequested(object? sender, NowQuickControl control)
    {
        try
        {
            await OnNowLimitEditRequestedCoreAsync(sender, control);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-now-limit-edit-requested", exception,
                () => ShowFailureNotice("on-now-limit-edit-requested", Localized("AsyncActionFailed", "That did not finish. Check the car's status before trying again. Details are in the log.")));
        }
    }

    private async Task OnNowLimitEditRequestedCoreAsync(object? sender, NowQuickControl control)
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
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
            Title = label,
            Content = field,
            PrimaryButtonText = Localized("Save", "Save"),
            CloseButtonText = Localized("Cancel", "Cancel"),
            IsPrimaryButtonEnabled = false
        };
        DialogTheme.Apply(dialog);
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
    private void ShowControlReceipt(NowQuickControl control, CommandMessage message)
    {
        controlReceipts[control] = message;
        controlReceiptShownAt = DateTimeOffset.UtcNow;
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
            if (message is null)
            {
                commandNoticeTimer?.Stop();
            }
            else
            {
                commandNoticeTimer ??= DispatcherQueue.CreateTimer();
                commandNoticeTimer.Stop();
                commandNoticeTimer.Interval = TimeSpan.FromSeconds(45);
                commandNoticeTimer.IsRepeating = false;
                commandNoticeTimer.Tick -= OnCommandNoticeExpired;
                commandNoticeTimer.Tick += OnCommandNoticeExpired;
                commandNoticeTimer.Start();
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("command-notice", exception);
        }
    }

    private void OnCommandNoticeExpired(
        Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        ShowCommandNotice(null);
        ClearControlFeedback();
    }

    private void ClearControlFeedback()
    {
        if (controlReceipts.Count == 0)
        {
            return;
        }

        controlReceipts.Clear();
        if (FindPage<NowPage>() is { } now && lastNowSnapshot is { } current)
        {
            ApplyNow(now, current);
        }
    }

    private CommandMessage MessageFor(
        CommandCase command, CommandResult result, string? providerError,
        ProviderCommandStage stage = ProviderCommandStage.Delivered)
    {
        var observable = CommandObservation.CanObserve(command);
        var text = result.Status == CommandStatus.Delivered
            ? stage switch
            {
                ProviderCommandStage.Accepted => observable
                    ? Localized("QuickControlServiceAccepted",
                        "The vehicle service accepted the command.")
                    : Localized("QuickControlAccepted",
                        "The car service accepted this. Hisingen cannot confirm it from the car."),
                ProviderCommandStage.Completed => observable
                    ? Localized("QuickControlCompleted", "The vehicle completed the command.")
                    : Localized("QuickControlCompleted", "The vehicle completed the command."),
                _ => observable
                    ? Localized("QuickControlDelivered", "The command was delivered to the vehicle.")
                    : Localized("QuickControlSent", "Sent to the car. It has not confirmed yet.")
            }
            : ReceiptWords(result.Status, providerError);
        return observable && result.Status is CommandStatus.Delivered or CommandStatus.UnknownOutcome
            ? new CommandMessage(text, result.ReceiptId, result.Status == CommandStatus.Delivered)
            : new CommandMessage(text, CardText: CardOutcomeOf(result.Status, providerError) is { } card
                ? CardText(card)
                : null);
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
        if (controlReceipts.Count > 0
            && DateTimeOffset.UtcNow - controlReceiptShownAt > TimeSpan.FromSeconds(45))
        {
            controlReceipts.Clear();
        }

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

        public ProviderCommandStage LastStage { get; private set; } = ProviderCommandStage.Delivered;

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
            if (delivery.Accepted)
            {
                LastStage = delivery.Stage;
            }

            return delivery;
        }
    }
}
