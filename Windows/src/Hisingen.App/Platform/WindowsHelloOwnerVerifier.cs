using System.Text.Json;
using Hisingen.App.Views;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;
using Windows.Security.Credentials.UI;

namespace Hisingen.App.Platform;

/// <summary>
/// Windows equivalent of the macOS device-owner confirmation in RemoteActionAuthorizer: asks
/// Windows Hello to verify the current user in a prompt owned by the host window. The host supplies
/// a reader for the require-biometrics preference and may supply a short vehicle label; this
/// adapter never opens PreferencesStore. Availability is checked before every prompt. A missing,
/// unconfigured, disabled or busy device, a missing window or a failed check reports "verification
/// unavailable" and refuses; none of them can be mistaken for a verified owner.
/// </summary>
public sealed class WindowsHelloOwnerVerifier : IOwnerVerifier
{
    private static readonly TimeSpan ChallengeTimeout = TimeSpan.FromSeconds(90);
    private const string Prompt = "Confirm this remote command with Windows Hello.";

    private readonly IntPtr hwnd;
    private readonly DeviceOwnerVerifier policy;
    private readonly Func<TripHistoryScope, string?>? vehicleLabel;
    private int challengeInProgress;

    private static string VerificationIdentifier(string key, string fallback) => key;

    public WindowsHelloOwnerVerifier(
        IntPtr hwnd, Func<bool> requireForEveryCommand, Func<TripHistoryScope, string?>? vehicleLabel = null)
    {
        this.hwnd = hwnd;
        this.vehicleLabel = vehicleLabel;
        policy = new DeviceOwnerVerifier(requireForEveryCommand,
            token => ChallengeAsync(hwnd, Prompt, token),
            (request, token) => ChallengeAsync(hwnd, PromptFor(request), token));
    }

    public bool RequiredForEveryCommand => policy.RequiredForEveryCommand;

    /// <summary>True only when the prompt has a real owner window. A CLI-only process has none.</summary>
    public bool HasOwnerWindow => hwnd != IntPtr.Zero;

    /// <summary>The last answer, including the honest unavailable cases. Safe to display as-is.</summary>
    public OwnerVerificationResult LastResult { get; private set; } =
        new(OwnerVerificationState.NotChecked, "not-checked");

    /// <summary>Notifies the host when verification becomes unavailable or succeeds.</summary>
    public event EventHandler<OwnerVerificationResult>? ResultChanged;

    /// <summary>The prompt built for the most recent scoped verification, if one was requested.</summary>
    public string? PromptText { get; private set; }

    public Task<bool> VerifyAsync(CancellationToken cancellationToken) =>
        policy.VerifyAsync(cancellationToken);

    public Task<bool> VerifyAsync(CommandRequest request, CancellationToken cancellationToken) =>
        policy.VerifyAsync(request, cancellationToken);

    /// <summary>
    /// The exact Windows Hello text for a command. The shell may show the same text in its own
    /// confirmation dialog; only a masked vehicle suffix is ever included.
    /// </summary>
    public string PromptFor(CommandRequest request)
    {
        var prompt = Describe(request, vehicleLabel);
        PromptText = prompt;
        return prompt;
    }

    /// <summary>
    /// The localized prompt for a confirmation the authority already prepared. This is the shell
    /// entry point when the dialog has a <see cref="CommandConfirmationRequest"/> but not the
    /// underlying command request.
    /// </summary>
    public string PromptFor(CommandConfirmationRequest confirmation)
    {
        ArgumentNullException.ThrowIfNull(confirmation);
        var prompt = Compose(ActionName(confirmation.Case), confirmation.VinSuffix, null);
        PromptText = prompt;
        return prompt;
    }

    private static string Describe(CommandRequest request, Func<TripHistoryScope, string?>? vehicleLabel)
    {
        var label = string.Concat((vehicleLabel?.Invoke(request.Scope) ?? string.Empty)
            .Where(character => !char.IsControl(character)).Take(40)).Trim();
        return Compose(ActionName(request.Case), request.Scope.Vin, label);
    }

    private static string ActionName(CommandCase command) =>
        SettingsPage.Text($"RemoteCommand.{command}",
            JsonNamingPolicy.SnakeCaseLower.ConvertName(command.ToString()).Replace('_', ' '));

    private static string Compose(string action, string vin, string? label)
    {
        var suffix = CommandConfirmationRequest.SuffixOf(vin);
        var vehicle = string.IsNullOrWhiteSpace(label)
            ? CommandConfirmationRequest.DescribeVehicle(
                vin, SettingsPage.Text("RemoteCommandVehicleSuffix", CommandConfirmationRequest.VehicleSuffixTemplate))
            : $"{label} ({suffix})";
        return CommandConfirmationRequest.ComposePrompt(
            action, vehicle,
            SettingsPage.Text("RemoteCommandHelloPrompt", CommandConfirmationRequest.PromptTemplate));
    }

    private async Task<bool> ChallengeAsync(IntPtr hwnd, string prompt, CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref challengeInProgress, 1, 0) != 0)
        {
            Report(OwnerVerificationPolicy.FromAvailability(false,
                VerificationIdentifier("verification-busy", "verification busy")));
            return false;
        }

        if (hwnd == IntPtr.Zero)
        {
            Report(OwnerVerificationPolicy.FromAvailability(false, "no-owner-window"));
            Interlocked.Exchange(ref challengeInProgress, 0);
            return false;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(ChallengeTimeout);
        try
        {
            UserConsentVerifierAvailability availability;
            try
            {
                availability = await UserConsentVerifier.CheckAvailabilityAsync()
                    .AsTask(deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Report(cancellationToken.IsCancellationRequested
                    ? OwnerVerificationPolicy.FromChallenge(false, cancelled: true)
                    : OwnerVerificationPolicy.Failed(
                        VerificationIdentifier("availability-timeout", "availability timeout")));
                return false;
            }
            catch
            {
                // A COM failure or an unavailable API is not a verified device.
                Report(OwnerVerificationPolicy.Failed("availability-check-failed"));
                return false;
            }

            if (availability != UserConsentVerifierAvailability.Available)
            {
                Report(OwnerVerificationPolicy.FromAvailability(false, Reason(availability)));
                return false;
            }

            Report(OwnerVerificationPolicy.FromAvailability(true, "available"));
            UserConsentVerificationResult result;
            try
            {
                // RequestVerificationForWindowAsync is the HWND-bound desktop form of
                // RequestVerificationAsync; without the owner window the prompt can hide behind the app.
                result = await UserConsentVerifierInterop
                    .RequestVerificationForWindowAsync(hwnd, prompt)
                    .AsTask(deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Report(cancellationToken.IsCancellationRequested
                    ? OwnerVerificationPolicy.FromChallenge(false, cancelled: true)
                    : OwnerVerificationPolicy.Failed(
                        VerificationIdentifier("verification-timeout", "verification timeout")));
                return false;
            }
            catch
            {
                Report(OwnerVerificationPolicy.Failed("verification-failed"));
                return false;
            }

            var verified = result == UserConsentVerificationResult.Verified;
            // The dialog's own Canceled answer is a cancellation even when the caller's token is
            // still live; the host must not show it as a refusal by the owner.
            var cancelled = result == UserConsentVerificationResult.Canceled
                || cancellationToken.IsCancellationRequested;
            var answer = OwnerVerificationPolicy.FromChallenge(verified, cancelled);
            Report(answer);
            return answer.Success;
        }
        finally
        {
            Interlocked.Exchange(ref challengeInProgress, 0);
        }
    }

    private void Report(OwnerVerificationResult result)
    {
        LastResult = result;
        ResultChanged?.Invoke(this, result);
    }

    private static string Reason(UserConsentVerifierAvailability availability) => availability switch
    {
        UserConsentVerifierAvailability.DeviceNotPresent => "device-not-present",
        UserConsentVerifierAvailability.NotConfiguredForUser => "not-configured",
        UserConsentVerifierAvailability.DisabledByPolicy => "disabled-by-policy",
        UserConsentVerifierAvailability.DeviceBusy => "device-busy",
        _ => "unavailable"
    };
}
