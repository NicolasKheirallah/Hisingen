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
    // Mirrors the stored remote-control consent into the command authority. A missing or unreadable
    // preference reads as not granted, so remote commands stay denied.
    /// <summary>The live Polestar sender, or null (every command refused) without a provider.</summary>
    private IProviderCommandSink? PolestarCommands()
    {
        if (polestarProvider is not { } provider)
        {
            return null;
        }

        // The Developer Portal is telemetry-only. No command surface is exposed for it.
        if (provider.Mode == PolestarMode.DataPortal)
        {
            return null;
        }

        if (polestarCommandClient is not { } client)
        {
            return null;
        }

        return new PolestarLiveCommandSink(client,
            (account, needsCommandClient, token) =>
                provider.CommandTokensAsync(account, needsCommandClient, token));
    }

    private static readonly IReadOnlySet<CommandCase> NoPolestarCapabilities = new HashSet<CommandCase>();

    private IReadOnlySet<CommandCase> PolestarCapabilitiesFor(TripHistoryScope scope) =>
        polestarCommandCapabilities is { } cached && cached.CanUseFor(scope, DateTimeOffset.UtcNow)
            ? cached.Profile.Supported : NoPolestarCapabilities;

    private IReadOnlySet<CommandCase> CommandCapabilitiesFor(TripHistoryScope scope) =>
        scope.Provider == PolestarProvider.ProviderName
            ? PolestarCapabilitiesFor(scope)
            : volvoCommandCapabilities is { } cached && cached.IsCurrent(scope, DateTimeOffset.UtcNow)
                ? cached.Commands : NoPolestarCapabilities;

    private async Task<bool> RefreshPolestarCommandCapabilitiesAsync(TripHistoryScope scope, CancellationToken token)
    {
        try
        {
            if (scope.Provider != PolestarProvider.ProviderName || session?.SelectedScope() != scope
                || polestarProvider is not { } provider || polestarCommandClient is not { } client
                || !TryGetPreference(PreferenceKeys.RemoteControlsConsent, false)
                || (polestarCommandCapabilities is { } cached && cached.Scope == scope
                    && !cached.IsRefreshDue(DateTimeOffset.UtcNow)))
            {
                return false;
            }

            var tokens = await provider.CommandTokensAsync(
                    scope.AccountId, provider.HasCommandGrant(scope.AccountId), token)
                .ConfigureAwait(false);
            var profile = await client.ReadCommandProfileAsync(
                    scope.Vin, tokens.AccessToken, tokens.CommandToken, token)
                .ConfigureAwait(false);
            if (!token.IsCancellationRequested && session?.SelectedScope() == scope)
            {
                polestarCommandCapabilities = new(scope, DateTimeOffset.UtcNow, profile);
                polestarCapabilityFailure = null;
                return true;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!token.IsCancellationRequested && session?.SelectedScope() == scope)
            {
                polestarCapabilityFailure = scope;
                if (exception is not (HttpRequestException or IOException or TimeoutException
                    or PolestarCommandProfileUnavailableException or CommandOutcomeUnknownException))
                {
                    polestarCommandCapabilities = null;
                }
            }

            StartupLog.Write("polestar-command-capabilities", exception);
            return true;
        }

        return false;
    }

    private void SyncRemoteCommandCapabilities(bool consent)
    {
        if (commands is null)
        {
            return;
        }

        if (session?.SelectedScope() is not { } scope)
        {
            commands.ClearSelection();
            return;
        }

        try
        {
            commands.Select(scope.Provider, scope.AccountId, scope.Vin);
            // The grant matrix is per command: a Polestar charging, timer or OTA control only
            // needs the ordinary read grant, so the command-client authorization must not hide it.
            var supported = consent
                && (scope.Provider == ProviderRegistry.PolestarProviderName
                    || scope.Provider == ProviderRegistry.VolvoProviderName)
                ? CommandCapabilitiesFor(scope) : NoPolestarCapabilities;
            commands.SetCapabilities(scope, supported.Select(command => command.ToString()));
        }
        catch (Exception exception)
        {
            commands.SetCapabilities(scope, Array.Empty<string>());
            StartupLog.Write("remote-capabilities", exception);
        }
    }

    private void SyncRemoteCommandConsent()
    {
        if (commands is null)
        {
            return;
        }

        bool granted;
        try
        {
            granted = preferences?.Get(PreferenceKeys.RemoteControlsConsent) ?? false;
        }
        catch (Exception exception)
        {
            StartupLog.Write("remote-consent", exception);
            granted = false;
        }

        commands.SetOptIn(CommandAuthority.RemoteCommandsFeature, granted);
        var enabledRemote = new HashSet<string>(
            preferences?.Get(PreferenceKeys.EnabledRemoteFeatures) ?? PreferenceKeys.EnabledRemoteFeatures.Default,
            StringComparer.Ordinal);
        foreach (var feature in AppFeatures.Remote)
        {
            var id = AppFeatures.Id(feature);
            commands.SetOptIn(id, granted && enabledRemote.Contains(id));
        }

        SyncRemoteCommandCapabilities(granted);
    }

    // Without a preference store the stricter setting applies.
    private bool RequireOwnerForEveryCommand() =>
        preferences?.Get(PreferenceKeys.RequireBiometricsForRemoteControls) ?? true;
}
