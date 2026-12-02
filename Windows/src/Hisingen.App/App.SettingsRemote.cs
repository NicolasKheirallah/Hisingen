using Hisingen.App.Views.Settings;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;

namespace Hisingen.App;

public sealed partial class App
{
    internal (string Status, IReadOnlyList<AuthorizationScopeSummary> Grants) ReadSettingsRemoteStatus()
    {
        if (session?.SelectedScope() is not { } scope)
        {
            return (Localized("Settings.RemoteFeatures.SelectCar", "Sign in and select a car to authorize remote commands."), []);
        }

        AuthorizationScopeSummary[] grants;
        bool hasGrant;
        int? available;
        try
        {
            if (scope.Provider == PolestarProvider.ProviderName && polestarProvider is { } polestar)
            {
                hasGrant = polestar.HasCommandGrant(scope.AccountId);
                grants = [new(scope.Provider, Localized("Settings.RemoteStatus.CommandGrant", "Command sign-in"), hasGrant, false)];
                available = polestarCommandCapabilities is { } profile
                    && profile.CanUseFor(scope, DateTimeOffset.UtcNow)
                    ? profile.Profile.Supported.Count(command =>
                        commandSink?.Supports(command, scope) == true) : null;
            }
            else if (scope.Provider == ProviderRegistry.VolvoProviderName && volvoProvider is { } volvo)
            {
                grants = volvo.StoredCommandScopes(scope.AccountId)
                    .Select(grant => new AuthorizationScopeSummary(scope.Provider, grant, true,
                        VolvoScopes.RestrictedScopes.Contains(grant, StringComparer.Ordinal)))
                    .ToArray();
                hasGrant = grants.Length > 0;
                available = volvoCommandCapabilities is { } profile && profile.IsCurrent(scope, DateTimeOffset.UtcNow)
                    ? profile.Commands.Count(command =>
                        commandSink?.Supports(command, scope) == true) : null;
            }
            else
            {
                return (Localized("Settings.RemoteStatus.Unavailable", "Remote authorization status is unavailable."), []);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or System.Security.Cryptography.CryptographicException)
        {
            return (Localized("Settings.RemoteStatus.Unavailable", "Remote authorization status is unavailable."), []);
        }

        if (!TryGetPreference(PreferenceKeys.RemoteControlsConsent, false))
        {
            return (Localized("Settings.RemoteStatus.Off", "Remote commands are off on this PC."), grants);
        }

        if (!hasGrant)
        {
            return (Localized("Settings.RemoteStatus.NeedsGrant",
                "Remote commands are enabled on this PC. Authorize the selected account to use them."), grants);
        }

        return (available switch
        {
            null when polestarCapabilityFailure == scope => PolestarCapabilityFailureText(),
            null => Localized("Settings.RemoteStatus.Waiting",
                "Remote commands are enabled and the account is authorized. Checking the car’s supported commands."),
            0 => Localized("Settings.RemoteStatus.NoCommands",
                "Remote commands are enabled, but no commands are available for this car and account."),
            _ => Localized("Settings.RemoteStatus.Available",
                "Remote commands are enabled for this car and account: {0} available", available.Value)
        }, grants);
    }

    internal string? CommandDiscoveryBlocker() =>
        session?.SelectedScope() is { } scope && polestarCapabilityFailure == scope
            && (polestarCommandCapabilities is not { } last || !last.CanUseFor(scope, DateTimeOffset.UtcNow))
            ? PolestarCapabilityFailureText()
            : null;

    private string PolestarCapabilityFailureText() =>
        Localized("Settings.RemoteStatus.Retry",
            "Remote commands are enabled, but Polestar’s supported-command check failed. Refresh to try again.");
}
