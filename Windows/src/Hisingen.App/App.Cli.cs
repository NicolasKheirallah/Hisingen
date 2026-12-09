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
    /// <summary>Prints the running instance's reply on this launch's console and returns its exit code.</summary>
    private static async Task<int> AwaitForwardedReplyAsync(CliReplyListener listener)
    {
        try
        {
            var reply = await listener.ReceiveAsync(CliReplyTimeout);
            if (reply is null)
            {
                await Console.Error.WriteLineAsync(
                    AppStrings.Get("CliUnreadableReply",
                        "The running app sent an unreadable reply. Check the app before trying the command again."));
                return (int)CliEntryPoint.ExitCode.UnknownOutcome;
            }

            await Console.Out.WriteAsync(reply.Stdout);
            await Console.Error.WriteAsync(reply.Stderr);
            return reply.ExitCode;
        }
        catch (OperationCanceledException)
        {
            await Console.Error.WriteLineAsync(
                "No reply came from the running app; the command may still have been sent.");
            return (int)CliEntryPoint.ExitCode.UnknownOutcome;
        }
        catch (Exception exception)
        {
            StartupLog.Write("cli-reply", exception);
            return (int)CliEntryPoint.ExitCode.UnknownOutcome;
        }
    }

    /// <summary>Runs a forwarded command in this running instance and sends its reply to the waiting launch.</summary>
    private async Task HandleForwardedCliAsync(
        string[] forwarded, string replyPipe, CancellationToken hostCancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(hostCancellation);
        timeout.CancelAfter(CliDispatchTimeout);
        if (!await cliDispatchGate.WaitAsync(0, timeout.Token))
        {
            _ = await CliReplySender.SendAsync(
                replyPipe,
                new CliReply(
                    (int)CliEntryPoint.ExitCode.NotSent,
                    string.Empty,
                    Localized("CliDispatchPending",
                        "Another command is still pending. Check its status before trying again.")),
                timeout.Token);
            return;
        }

        try
        {
            if (!await startupReady.Task.WaitAsync(timeout.Token))
            {
                throw new InvalidOperationException(nameof(startupReady));
            }

            var output = new StringWriter();
            var error = new StringWriter();
            var code = await RunCliInvocationAsync(forwarded, output, error, timeout.Token);
            if (!await CliReplySender.SendAsync(
                replyPipe, new CliReply(code, output.ToString(), error.ToString()), timeout.Token))
            {
                StartupLog.Write("cli-reply", new IOException("The waiting launch closed its reply."));
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("cli-forward", exception);
            using var replyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            _ = await CliReplySender.SendAsync(
                replyPipe,
                new CliReply(
                    (int)CliEntryPoint.ExitCode.UnknownOutcome,
                    string.Empty,
                    Localized("CliHandoffInterrupted",
                        "The app could not confirm the command outcome. Check it before trying again.")),
                replyTimeout.Token);
        }
        finally
        {
            cliDispatchGate.Release();
        }
    }

    private async Task StartCliCommandHostAsync()
    {
        try
        {
            cliCommandHost = CliCommandHost.Start(HandleForwardedCliAsync);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            cliCommandHostUnavailable = !await cliCommandHost.Ready.WaitAsync(timeout.Token);
        }
        catch (Exception exception)
        {
            StartupLog.Write("cli-host-start", exception);
            cliCommandHostUnavailable = true;
        }
    }

    /// <summary>
    /// Runs one command-line invocation when the process was launched with a `cli` or `send`
    /// argument and a car is selected. Without either, the GUI path continues unchanged. Every
    /// credential and receipt decision stays in the dispatcher and authority; only a fixed verdict
    /// sentence reaches the console.
    /// </summary>
    private async Task<int> RunCliInvocationAsync(
        string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        if (commands is null || commandSink is null || session?.SelectedScope() is not { } scope)
        {
            await error.WriteLineAsync("No vehicle is selected.");
            return (int)CliEntryPoint.ExitCode.NotSent;
        }

        try
        {
            // A window-bound verifier still asks Windows Hello in the running app. Headless, no
            // prompt can own itself: the dispatcher has already refused the write unless
            // --confirm was supplied, so that explicit flag is the confirmation here.
            var verifier = ownerVerifier is WindowsHelloOwnerVerifier { HasOwnerWindow: true } hello
                ? (IOwnerVerifier)hello
                : new CommandLineOwnerVerifier(
                    ownerVerifier?.RequiredForEveryCommand ?? RequireOwnerForEveryCommand());
            var transport = new ProviderCommandTransport(scope, commandSink, CredentialGrant.Write);
            // The fleet list lets --vin accept a suffix or the reader's name as well as a full VIN.
            var fleet = providers?.Fleet.Vehicles ?? Array.Empty<Hisingen.Persistence.Refresh.FleetVehicle>();
            var vehicles = fleet.Select(vehicle => new CliVehicleReport(
                vehicle.Scope.Vin,
                string.IsNullOrWhiteSpace(vehicle.Label) ? vehicle.Scope.Vin : vehicle.Label,
                Brand: string.Equals(vehicle.Scope.Provider,
                    Hisingen.Persistence.Refresh.ProviderRegistry.VolvoProviderName,
                    StringComparison.OrdinalIgnoreCase) ? "Volvo" : "Polestar",
                Selected: string.Equals(vehicle.Scope.Vin, scope.Vin, StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            var dispatcher = new CliDispatcher(
                commands, verifier, transport, scope,
                new CliHostState(vehicles, scope),
                commandCompleted: (request, result) => FileNowCommand(request.Scope, result, request));
            return await CliEntryPoint.RunAsync(args, dispatcher, output, error, cancellationToken);
        }
        catch (Exception exception)
        {
            StartupLog.Write("cli", exception);
            await error.WriteLineAsync("The command could not be completed.");
            return (int)CliEntryPoint.ExitCode.Failure;
        }
    }
}
